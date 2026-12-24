using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;

namespace Worship;

public sealed partial class Stage
{
    private DisplaySettings display;

    private string ProjectorStatus => projectorState switch
    {
        { Mine: true } => UiStrings.YouControlTheProjector,
        { Controller: { } name } => UiStrings.Projector + " • " + name,
        _ => UiStrings.NoProjectorController
    };

    private static Screen[] OtherScreens(Window window)
    {
        var current = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        return window.Screens.All.Where(s => s.Bounds != current?.Bounds).ToArray();
    }

    private static string MonitorId(Screen screen) => $"{screen.DisplayName} @ {screen.Bounds.X},{screen.Bounds.Y}";

    internal static Screen? TargetScreen(Window window, string monitor) =>
        monitor == DisplaySettings.NoMonitor ? null :
            OtherScreens(window).FirstOrDefault(s => monitor.Length == 0 || MonitorId(s) == monitor);

    private bool HasOutput(string monitor) => TabletDisplay?.Selected(monitor) ??
        (Main is { } main && TargetScreen(main, monitor) != null);

    private OutputScreen[] OutputScreens()
    {
        if (TabletDisplay is { } tablet)
        {
            return tablet.Screen is { } output ? [output] : [];
        }

        if (Main is not { } window)
        {
            return [];
        }

        return OtherScreens(window).Select((s, i) => new OutputScreen(MonitorId(s),
            $"{s.DisplayName ?? UiStrings.Screen + " " + (i + 1)}   •   {s.Bounds.Width} × {s.Bounds.Height}   ({s.Bounds.X}, {s.Bounds.Y})",
            (double)s.Bounds.Width / Math.Max(1, s.Bounds.Height))).ToArray();
    }

    private static ComboBox LinePicker(int count, Action<int> changed) =>
        Choice(UiStrings.LinesPerSlide,
            [UiStrings.WholeVerse, .. Enumerable.Range(1, DisplaySettings.MaxLinesPerSlide).Select(n => n.ToString())], count, changed);

    private void RegroupVerse(int count)
    {
        if (projectionSelection is { WholeSong: false } verse)
        {
            projectionSelection = verse with
            {
                LineCount = count,
                LineStart = count == 0 ? 0 : verse.LineStart / count * count
            };
        }
    }

    private void ExternalDisplay() => ExternalDisplay(false);

    private void ExternalDisplay(bool startOnSave)
    {
        var draft = display with
        {
            SongStyles = new(display.SongStyles)
        };
        var pictures = new ProjectionPictures(profile);
        bool closed = false;
        // Keep the style preview on the original song while the group changes cues.
        var example = display.Slide(list, shared, projectorState, wholeSong);
        if (example.SongId == null)
        {
            example = display.Slide(list, null, null, wholeSong);
        }

        var song = example.SongId;
        var selected = list.Items.FirstOrDefault(e => e.Song.Id == song)?.Song;
        bool custom = song.HasValue && draft.SongStyles.ContainsKey(song.Value);
        int tab = 0;
        var screenList = OutputScreens();

        var slide = new ProjectionSlide { Height = 1080 };
        var miniature = new Viewbox { Child = slide, Stretch = Stretch.Uniform };
        var caption = Text("", 14, bold: true);
        var preview = new Border { Background = Brush.Parse("#DFE8F0"), CornerRadius = new(8), Child = miniature, ClipToBounds = true };
        var fields = new StackPanel { Spacing = 9, Margin = new(0, 2, 10, 0) };
        var scroll = Scroll(fields);
        var tabs = new Grid { ColumnDefinitions = new("*,*,*,*") };
        var scope = Text("", 13, "#47627A");
        var style = draft.StyleFor(song);
        var help = Explanation("");
        var fits = new[] { UiStrings.FillAndCrop, UiStrings.FitInside, UiStrings.Stretch };
        bool logoPreview = false;
        void Refresh()
        {
            var target = screenList.FirstOrDefault(s => draft.Monitor == "" || s.Id == draft.Monitor);
            slide.Width = target == null ? 1920 : 1080d * target.Aspect;
            // Preview the verse grouping without sending a cue or changing the live output.
            var content = tab == 3 ? draft.Slide(list, null, null, false) : example;
            if (tab != 3 && selected != null)
            {
                content = content with
                {
                    Credit = draft.Credit(selected)
                };
            }

            var look = tab == 3 ? draft.StyleFor(content.SongId) : style;
            if (content.SongId == null)
            {
                content = new(UiStrings.SampleLineOne + "\n" + UiStrings.SampleLineTwo,
                    draft.Ccli.Length > 0 ? $"CCLI #{draft.Ccli}   •   {UiStrings.SampleTitle}   •   {UiStrings.Author}" : "");
                caption.Text = UiStrings.SampleSlide;
            }
            else
            {
                caption.Text = content.SongId == song ? selected?.Chart.Title : list.Items.FirstOrDefault(e => e.Song.Id == content.SongId)?.Song.Chart.Title;
            }

            if (logoPreview && draft.Logo is Guid logo)
            {
                look = new()
                {
                    Background = Backdrop.Image,
                    Picture = logo,
                    Fit = draft.LogoFit,
                    Darken = 0
                };
                content = new("", "", Guid.Empty);
                caption.Text = UiStrings.LogoPreview;
            }

            slide.Present(content, look, pictures.Get(look, content.SongId));
            scope.Text = tab == 3 ? UiStrings.OutputSettingsApplyToThisDevice : custom ? UiStrings.OnlyThisSongUsesTheseChanges : UiStrings.DefaultForSongsWithoutAnOverride;
            help.Text = draft.Monitor == DisplaySettings.NoMonitor
                ? UiStrings.NoDisplayHint
                : UiStrings.BlankDisplayHint;
        }

        void ChangeStyle(ProjectionStyle next)
        {
            style = next;
            if (custom && song.HasValue)
            {
                draft.SongStyles[song.Value] = style;
            }
            else
            {
                draft = draft with
                {
                    Style = style
                };
            }

            Refresh();
        }

        void TextPage()
        {
            var size = Adjust(UiStrings.LyricFontSize, style.FontSize, ProjectionStyle.MinFontSize, ProjectionStyle.MaxFontSize, n => ChangeStyle(style with { FontSize = n }));
            size.IsEnabled = !style.AutoSize;
            var auto = Toggle(UiStrings.AutoFontSize, style.AutoSize, on =>
            {
                size.IsEnabled = !on;
                ChangeStyle(style with
                {
                    AutoSize = on
                });
            });
            fields.Children.Add(auto);
            fields.Children.Add(Pair(size, Adjust(UiStrings.CreditFontSize, style.CreditSize, ProjectionStyle.MinCreditSize, ProjectionStyle.MaxCreditSize, n => ChangeStyle(style with { CreditSize = n }))));
            fields.Children.Add(Explanation(UiStrings.AutomaticFontSizeHint));
            fields.Children.Add(Pair(
                Labeled(UiStrings.Horizontal, Choice(UiStrings.HorizontalAlignment, [UiStrings.Left, UiStrings.Centre, UiStrings.Right], style.Horizontal, n => ChangeStyle(style with { Horizontal = n }))),
                Labeled(UiStrings.Vertical, Choice(UiStrings.VerticalAlignment, [UiStrings.Top, UiStrings.Middle, UiStrings.Bottom], style.Vertical, n => ChangeStyle(style with { Vertical = n })))));
            fields.Children.Add(Adjust(UiStrings.ExtraLineSpacing, style.LineSpacing, 0, ProjectionStyle.MaxLineSpacingPercent, n => ChangeStyle(style with { LineSpacing = n }), "%"));
            fields.Children.Add(Text(UiStrings.ScreenMargins, 16, bold: true));
            fields.Children.Add(Pair(
                Adjust(UiStrings.Left, style.Left, 0, ProjectionStyle.MaxMarginPercent, n => ChangeStyle(style with { Left = n }), "%"),
                Adjust(UiStrings.Right, style.Right, 0, ProjectionStyle.MaxMarginPercent, n => ChangeStyle(style with { Right = n }), "%")));
            fields.Children.Add(Pair(
                Adjust(UiStrings.Top, style.Top, 0, ProjectionStyle.MaxMarginPercent, n => ChangeStyle(style with { Top = n }), "%"),
                Adjust(UiStrings.Bottom, style.Bottom, 0, ProjectionStyle.MaxMarginPercent, n => ChangeStyle(style with { Bottom = n }), "%")));
        }

        void AppearancePage()
        {
            var fonts = FontManager.Current.SystemFonts.Select(f => f.Name).Append(style.Font)
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Order().Prepend(UiStrings.AppDefault).ToArray();
            var fontPicker = Choice(UiStrings.Typeface, fonts, Math.Max(0, Array.IndexOf(fonts, style.Font)),
                n => ChangeStyle(style with { Font = n == 0 ? "" : fonts[n] }));
            fields.Children.Add(Labeled(UiStrings.Typeface, fontPicker));
            fields.Children.Add(Toggle(UiStrings.BoldLyrics, style.Bold, on => ChangeStyle(style with { Bold = on })));
            fields.Children.Add(Toggle(UiStrings.ShowCreditsWhenACCLINumberIsSet, style.ShowCredits, on => ChangeStyle(style with { ShowCredits = on })));
            fields.Children.Add(Colour(UiStrings.TextColour, style.TextColor, c => ChangeStyle(style with { TextColor = c })));
            fields.Children.Add(Pair(
                Toggle(UiStrings.Outline, style.Outline, on => ChangeStyle(style with { Outline = on })),
                Toggle(UiStrings.Shadow, style.Shadow, on => ChangeStyle(style with { Shadow = on }))));
            fields.Children.Add(Colour(UiStrings.OutlineAndShadowColour, style.EdgeColor, c => ChangeStyle(style with { EdgeColor = c })));
            fields.Children.Add(Pair(
                Adjust(UiStrings.ShadowDepth, style.ShadowDepth, 0, ProjectionStyle.MaxShadowDepth, n => ChangeStyle(style with { ShadowDepth = n })),
                Adjust(UiStrings.Direction, style.ShadowDirection, 0, ProjectionStyle.MaxShadowDegrees, n => ChangeStyle(style with { ShadowDirection = n }), "°")));
        }

        async Task ChoosePicture(bool logo)
        {
            if (TopLevel.GetTopLevel(this) is not { } top)
            {
                return;
            }

            var id = await pictures.Choose(top.StorageProvider);
            if (closed)
            {
                pictures.Dispose();
                return;
            }

            if (id == null)
            {
                return;
            }

            if (logo)
            {
                draft = draft with
                {
                    Logo = id
                };
            }
            else
            {
                ChangeStyle(style with
                {
                    Picture = id,
                    Background = Backdrop.Image
                });
            }

            Build(tab);
            logoPreview = logo;
            Refresh();
        }

        void BackgroundPage()
        {
            fields.Children.Add(Labeled(UiStrings.Background, Choice(UiStrings.ProjectionBackground, [UiStrings.SolidColour, UiStrings.UseSongSheetBackground, UiStrings.CustomImage],
                (int)style.Background, n => { ChangeStyle(style with { Background = (Backdrop)n }); Build(tab); })));
            fields.Children.Add(Colour(UiStrings.BackgroundColour, style.BackgroundColor, c => ChangeStyle(style with { BackgroundColor = c })));
            if (style.Background == Backdrop.Image)
            {
                fields.Children.Add(TaskButton(style.Picture == null ? UiStrings.ChooseImage : UiStrings.ChangeImage, () => ChoosePicture(false), "image-square"));
            }

            if (style.Background != Backdrop.Solid)
            {
                fields.Children.Add(Labeled(UiStrings.ImageFit, Choice(UiStrings.ImageFit, fits, (int)style.Fit, n => ChangeStyle(style with { Fit = (PictureFit)n }))));
                fields.Children.Add(Adjust(UiStrings.DarkenImage, style.Darken, 0, ProjectionStyle.MaxDarkenPercent, n => ChangeStyle(style with { Darken = n }), "%"));
            }

            fields.Children.Add(Text(UiStrings.StandbyLogo, 16, bold: true));
            fields.Children.Add(Explanation(UiStrings.ProjectionPictureHint));
            var actions = Row(TaskButton(draft.Logo == null ? UiStrings.ChooseLogo : UiStrings.ChangeLogo, () => ChoosePicture(true), "image-square"));
            if (draft.Logo != null)
            {
                actions.Children.Add(Btn(UiStrings.Preview, () => { logoPreview = !logoPreview; Refresh(); }, light: true));
                actions.Children.Add(Btn(UiStrings.Remove, () => { draft = draft with { Logo = null }; Build(tab); }, light: true));
                fields.Children.Add(Choice(UiStrings.LogoFit, fits, (int)draft.LogoFit, n => { draft = draft with { LogoFit = (PictureFit)n }; logoPreview = true; Refresh(); }));
            }

            fields.Children.Add(actions);
        }

        void OutputPage()
        {
            if (Main != null || TabletDisplay != null)
            {
                var monitors = new List<string> { DisplaySettings.NoMonitor, "" };
                var labels = new List<string> { UiStrings.None, UiStrings.AutomaticFirstOtherScreen };
                monitors.AddRange(screenList.Select(s => s.Id));
                labels.AddRange(screenList.Select(s => s.Label));
                if (!monitors.Contains(draft.Monitor))
                {
                    monitors.Add(draft.Monitor);
                    labels.Add(UiStrings.Unavailable + " • " + draft.Monitor);
                }

                fields.Children.Add(Labeled(UiStrings.ProjectLyricsOn, Choice(UiStrings.ProjectionScreen, labels.ToArray(), monitors.IndexOf(draft.Monitor),
                    n => { draft = draft with { Monitor = monitors[n] }; Refresh(); })));
                if (screenList.Length == 0)
                {
                    fields.Children.Add(Explanation(TabletDisplay != null
                    ? UiStrings.ConnectDisplayHint
                    : UiStrings.NoExtendedDisplayDetected));
                }
            }

            fields.Children.Add(Labeled(UiStrings.LinesPerSlide, LinePicker(draft.LinesPerSlide,
                n => { draft = draft with { LinesPerSlide = n }; Refresh(); })));
            fields.Children.Add(Explanation(UiStrings.VerseLinesHint));
            fields.Children.Add(Toggle(UiStrings.UniformVerseSize, draft.UniformVerseSize,
                on => { draft = draft with { UniformVerseSize = on }; Refresh(); }));
            fields.Children.Add(help);
            if (Online)
            {
                fields.Children.Add(Text(ProjectorStatus, 14, "#08786E", true));
            }

            var number = new TextBox { Text = draft.Ccli, Watermark = UiStrings.LeaveBlankToHideCredits, MaxLength = DisplaySettings.MaxCcliLength };
            AutomationProperties.SetName(number, UiStrings.CCLILicenceNumber);
            number.TextChanging += (_, _) => { draft = draft with { Ccli = (number.Text ?? "").Trim().TrimStart('#').Trim() }; Refresh(); };
            fields.Children.Add(Labeled(UiStrings.CCLILicenceNumber, number));
            fields.Children.Add(Explanation(UiStrings.CcliFooterHint));
        }

        var reset = Btn(UiStrings.ResetStyle, null, light: true, icon: "arrows-clockwise");
        var active = new CheckBox { Content = UiStrings.CustomStyleForThisSong, IsChecked = custom };
        AutomationProperties.SetName(active, UiStrings.CustomStyleForThisSong);
        reset.Click += (_, _) => { ChangeStyle(new()); Build(tab); };
        active.IsCheckedChanged += (_, _) =>
        {
            if (!song.HasValue)
            {
                return;
            }

            custom = active.IsChecked == true;
            if (custom)
            {
                draft.SongStyles[song.Value] = style;
            }
            else
            {
                draft.SongStyles.Remove(song.Value);
            }

            style = draft.StyleFor(song);
            Build(tab);
        };
        HoverHint.SetTip(active, selected?.Chart.Title);
        void Build(int page)
        {
            tab = page;
            active.IsVisible = selected != null && tab != 3;
            reset.IsVisible = tab != 3;
            logoPreview = false;
            fields.Children.Clear();
            tabs.Children.Clear();
            scroll.Offset = default;
            string[] names = [UiStrings.SizeLayout, UiStrings.Appearance, UiStrings.Background, UiStrings.OutputCCLI];
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var b = Btn(names[i], () => Build(index), light: i != tab);
                b.Margin = new(2, 0);
                b.HorizontalAlignment = HorizontalAlignment.Stretch;
                b.Padding = new(3, 4);
                Grid.SetColumn(b, i);
                tabs.Children.Add(b);
            }

            switch (tab)
            {
                case 0:
                    TextPage();
                    break;
                case 1:
                    AppearancePage();
                    break;
                case 2:
                    BackgroundPage();
                    break;
                case 3:
                    OutputPage();
                    break;
            }

            Refresh();
        }

        void Save()
        {
            if (draft.Ccli.Any(c => !char.IsAsciiDigit(c)))
            {
                Build(3);
                error!.Text = UiStrings.InvalidCcliNumber;
                return;
            }

            if (startOnSave && draft.Monitor != DisplaySettings.NoMonitor && !HasOutput(draft.Monitor))
            {
                error!.Text = UiStrings.ChooseAConnectedExternalDisplay;
                return;
            }

            try
            {
                pictures.Save(draft);
                draft.Save(profile);
            }
            catch (Exception ex) { Fail(ex); return; }
            bool regroup = display.LinesPerSlide != draft.LinesPerSlide && Driving;
            if (regroup)
            {
                RegroupVerse(draft.LinesPerSlide);
            }

            display = draft;
            if (display.Monitor == DisplaySettings.NoMonitor)
            {
                localProjecting = false;
            }
            else if (startOnSave && !Online)
            {
                localProjecting = true;
            }

            if (display.Logo == null)
            {
                showLogo = false;
            }

            CloseDialog();
            Draw();
            if (regroup && Online)
            {
                RefreshLive();
            }
        }

        var scopeBox = Scroll(new StackPanel { Spacing = 6, Children = { caption, active, scope, reset } });
        var details = Layout("Auto,14,*", "*", (tabs, 0, 0), (scroll, 2, 0));
        var footer = Row(Btn(UiStrings.Cancel, CloseDialog, light: true), Btn(UiStrings.SaveSettings, Save, icon: "floppy-disk"));
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new(0, 16, 0, 0);
        var previewBox = new Border { Padding = new(14), CornerRadius = new(12), Background = Brush.Parse("#F1F6FA") };
        var body = new Grid();
        bool? compactLayout = null;
        void Arrange()
        {
            bool narrow = width < 930 && Bounds.Height >= 610;
            body.Height = Math.Clamp(Bounds.Height - 255, 175, narrow ? 570 : 530);
            preview.Height = narrow ? 130 : Math.Clamp(body.Height - 175, 90, 220);
            if (compactLayout == narrow)
            {
                return;
            }

            compactLayout = narrow;
            if (previewBox.Child is Grid old)
            {
                old.Children.Clear();
            }

            previewBox.Child = null;
            body.Children.Clear();
            body.RowDefinitions = new(narrow ? "Auto,14,*" : "*");
            body.ColumnDefinitions = new(narrow ? "*" : "4*,22,5*");
            previewBox.Child = narrow ? Layout("140", "*,14,*", (preview, 0, 0), (scopeBox, 0, 2))
                : Layout("Auto,14,*", "*", (preview, 0, 0), (scopeBox, 2, 0));
            Grid.SetRow(details, narrow ? 2 : 0);
            Grid.SetColumn(details, narrow ? 0 : 2);
            body.Children.AddRange([previewBox, details]);
        }

        void Resize(object? sender, SizeChangedEventArgs args) => Arrange();
        Arrange();
        SizeChanged += Resize;
        Build(startOnSave ? 3 : 0);
        Dialog(UiStrings.ExternalDisplay, body, () =>
        {
            refreshScreenOptions = null;
            SizeChanged -= Resize;
            closed = true;
            pictures.Dispose();
        }, back: Settings, footer: footer, maxWidth: 1030, scroll: false);
        refreshScreenOptions = () =>
        {
            screenList = OutputScreens();
            if (tab == 3)
            {
                Build(tab);
            }
            else
            {
                Refresh();
            }
        };
    }
}
